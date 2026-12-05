# Архитектура VideoRender.API

Сервис генерации MP4-видео из HTML+CSS+JS шаблонов: Playwright записывает анимацию страницы,
FFmpeg кодирует её в H.264 и микширует звук, MinIO хранит результат, SignalR транслирует прогресс,
вебхуки уведомляют внешние системы. Диаграммы — [Mermaid](https://mermaid.js.org/)
(рендерятся на GitHub и в большинстве Markdown-просмотрщиков).

## 1. Компоненты системы

```mermaid
flowchart LR
    subgraph Clients["Клиенты"]
        MAUI["MAUI-клиент<br/>Android / iOS / Windows"]
        HTTP["HTTP-клиент<br/>curl / .http / Scalar"]
    end

    subgraph API["VideoRender.Api — ASP.NET Core 10"]
        RC["RenderController<br/>sync / async / page / page/async / status"]
        TC["TemplatesController<br/>CRUD шаблонов"]
        HUB["SignalR RenderHub<br/>/hubs/render"]
        WHR["WebhookReceiverController<br/>тестовый приёмник"]
        Q["RenderJobQueue<br/>Channel + реестр состояний"]
        W["RenderWorker<br/>BackgroundService"]
        P["RenderPipeline<br/>оркестратор этапов"]
        TP["TemplatesProvider<br/>каталог шаблонов"]
        STORE["ITemplateStore<br/>Disk / PostgreSQL"]
    end

    subgraph Render["Рендеринг"]
        PW["Playwright Chromium<br/>HTML → WebM"]
        FF["FFmpeg<br/>WebM → MP4 (H.264 + AAC)"]
    end

    MINIO["MinIO S3<br/>бакет rendered-videos"]
    PG[("PostgreSQL<br/>таблица templates (опция)")]
    DISK[("wwwroot/templates<br/>файлы (по умолчанию)")]
    EXT["Внешний webhook-приёмник"]

    MAUI -->|REST| RC
    MAUI -->|SignalR| HUB
    MAUI --> TC
    HTTP --> RC
    RC --> Q
    RC --> TP
    Q --> W
    W --> P
    P --> PW
    P --> FF
    P --> MINIO
    W -->|прогресс / финал| HUB
    W -->|HMAC-SHA256| EXT
    EXT -.->|тестовая доставка| WHR
    TC --> TP
    TP --> STORE
    STORE --> DISK
    STORE --> PG
```

Ключевые решения:

- **Очередь на `Channel<RenderJob>`** (bounded, 200): HTTP-запросы не блокируются рендерингом;
  воркер читает задачи, `RenderPipeline` ограничивает параллелизм `SemaphoreSlim`
  (`Render:MaxConcurrentRenders`, по умолчанию 2).
- **Синхронный режим** — тот же конвейер, но запрос ждёт `TaskCompletionSource` до завершения.
- **Реестр состояний** очищается от завершённых задач старше `Render:JobRetentionMinutes`
  (защита от роста памяти).
- **Шрифты и ffmpeg** встроены в Docker-образ; Chromium устанавливается драйвером Playwright
  при сборке образа.

## 2. Асинхронный рендер

```mermaid
sequenceDiagram
    participant C as Клиент
    participant API as RenderController
    participant Q as RenderJobQueue
    participant W as RenderWorker
    participant P as RenderPipeline
    participant PW as Playwright
    participant FF as FFmpeg
    participant S3 as MinIO
    participant H as SignalR Hub
    participant WH as Webhook-приёмник

    C->>API: POST /api/render/async<br/>(template, data, width?, height?, quality?)
    API->>Q: EnqueueAsync(job)
    API-->>C: 202 Accepted (jobId, statusUrl)
    C->>H: SubscribeToJob(jobId)
    W->>Q: DequeueAsync
    W->>P: ExecuteAsync(job, state)
    Note over P: width/height заданы →<br/>__width/__height добавляются в data
    P->>PW: RenderToWebmAsync (viewport W×H)
    P-->>H: RenderProgressUpdated (RenderingHtml 10–60%)
    PW-->>P: .webm
    P->>FF: EncodeAsync (scale W×H, CRF по quality)
    P-->>H: RenderProgressUpdated (EncodingAudio 60–85%)
    FF-->>P: .mp4
    P->>S3: UploadVideoAsync + публичный URL
    P-->>H: RenderProgressUpdated (UploadingS3 85–95%)
    P-->>W: RenderJobResult
    W-->>H: RenderCompleted (jobId, videoUrl, ms, bytes)
    H-->>C: RenderCompleted
    W->>WH: POST webhook (если задан webhookUrl)<br/>X-Webhook-Signature: HMAC-SHA256
```

Fallback без SignalR: поллинг `GET /api/render/status/{jobId}`.

## 3. Синхронный рендер

```mermaid
sequenceDiagram
    participant C as Клиент
    participant API as RenderController
    participant Q as RenderJobQueue
    participant W as RenderWorker + Pipeline

    C->>API: POST /api/render/sync
    API->>Q: EnqueueAsync(job)
    API->>Q: WaitForCompletionAsync(jobId)
    W->>Q: Playwright → FFmpeg → MinIO
    W->>Q: Complete(result)
    Q-->>API: RenderJobResult
    API-->>C: 200 (videoUrl, fileSizeBytes, renderTimeMs)
    Note over API,C: ?asFile=true → 302 на presigned URL
```

## 4. Жизненный цикл задачи

```mermaid
stateDiagram-v2
    [*] --> Queued: EnqueueAsync
    Queued --> RenderingHtml: воркер взял задачу
    RenderingHtml --> EncodingAudio: webm готов
    EncodingAudio --> UploadingS3: mp4 готов
    UploadingS3 --> Completed: загружено в MinIO
    RenderingHtml --> Failed: ошибка / таймаут / отмена
    EncodingAudio --> Failed
    UploadingS3 --> Failed
    Completed --> [*]
    Failed --> [*]
```

Каждая смена стадии рассылается в SignalR-группу `job-{jobId}` и обновляет `progressPercent`.
Page-задачи (`POST /api/render/page/async`) проходят короткий путь `Queued → Completed | Failed`
без этапов рендеринга; результат — в `state.PageHtml`.

## 5. Хранение шаблонов и CRUD

```mermaid
flowchart TB
    CRUD["CRUD /api/templates<br/>GET / POST / PUT / DELETE"] --> TP["TemplatesProvider<br/>валидация + каталог в памяти"]
    TP -->|Provider=Disk| FILES["wwwroot/templates<br/>{name}.html + {name}.sample.json"]
    TP -->|Provider=Postgres| DB[("PostgreSQL<br/>templates(name, html, sample_json, updated_at)")]
    DB -->|материализация при старте и записи| CACHE["templates-cache<br/>локальные файлы для рендеринга"]
    FILES --> RENDER["Playwright<br/>открывает file:// URL"]
    CACHE --> RENDER
```

- Источник истины — выбранный `ITemplateStore`; локальные файлы всегда доступны для Playwright.
- При пустой БД встроенные шаблоны автоматически переносятся в PostgreSQL при первом старте.
- В Docker дисковые шаблоны живут в volume `templates-data`, БД — в `postgres-data`.

## 6. Страница предпросмотра (POST /api/render/page и /page/async)

```mermaid
flowchart LR
    REQ["templateName + data<br/>+ width? / height? + audioFileName?"] --> MERGE["MergeRenderDimensions<br/>data + __width / __height"]
    TPL["HTML шаблона"] --> INJ["Инъекция script после head:<br/>window.__renderData = JSON.parse(...)"]
    MERGE --> INJ
    AUDIO["wwwroot/audio/{file}"] -->|base64 data URI| EMB["audio autoplay loop controls<br/>перед закрывающим body"]
    INJ --> EMB
    EMB -->|page: по умолчанию| JSON["JSON-конверт<br/>html, pageSizeBytes, renderTimeMs"]
    EMB -->|page: ?asFile=true| HTML["text/html<br/>самодостаточная страница со звуком"]
    EMB -->|page/async: 202 + jobId| STATUS["GET /api/render/status/{jobId}<br/>поле pageHtml"]
```

Страница идентична стартовой странице видеорендера (та же инъекция данных), но генерируется
без Playwright/FFmpeg/MinIO. Если задан `audioFileName`, звук встраивается в страницу как
base64 data URI — страница самодостаточна и звучит без внешних файлов (controls + повторная
попытка autoplay по клику обходят политику браузеров). Используется клиентом для предпросмотра
(«📄 Страница»).

Асинхронный вариант — полная аналогия с видеорендером:

```mermaid
sequenceDiagram
    participant C as Клиент
    participant API as RenderController
    participant Q as RenderJobQueue
    participant W as RenderWorker
    participant P as RenderPipeline
    participant H as SignalR Hub

    C->>API: POST /api/render/page/async<br/>(template, data, audioFileName?, width?, height?)
    API->>Q: EnqueueAsync(job, IsPageJob=true)
    API-->>C: 202 Accepted (jobId, statusUrl)
    C->>H: SubscribeToJob(jobId)
    W->>Q: DequeueAsync
    W->>P: ExecuteAsync → ExecutePageJobAsync
    Note over P: BuildDataPage + встроенный звук<br/>(без Playwright/FFmpeg/MinIO)
    P->>P: state.PageHtml = HTML
    P-->>W: RenderJobResult
    W-->>H: RenderCompleted (jobId, videoUrl=null, ms, bytes)
    H-->>C: RenderCompleted
    C->>API: GET /api/render/status/{jobId}
    API-->>C: pageHtml (готовая страница)
    W->>C: Webhook (если задан webhookUrl)
```

## 7. Параметры видео

| Параметр | Тип | По умолчанию | Описание |
|---|---|---|---|
| `width` | int? | `Render:Width` (1280) | Ширина видео; чётное, 16–4096 |
| `height` | int? | `Render:Height` (720) | Высота видео; чётное, 16–4096 |
| `quality` | string? | `Ffmpeg:Crf` (20) | `low` → CRF 28, `medium` → CRF 23, `high` → CRF 18 |

Если `width`/`height` заданы, они добавляются в данные шаблона как `__width`/`__height`
(корень данных должен быть JSON-объектом) — шаблон может адаптировать вёрстку под размер.
Чётность обязательна из-за пиксельного формата `yuv420p`.

## 8. Развёртывание (Docker Compose)

```mermaid
flowchart TB
    subgraph compose["docker compose (deploy/docker-compose.yml)"]
        API["videorender-api<br/>ASP.NET Core + Chromium + ffmpeg<br/>:5000"]
        MINIO["videorender-minio<br/>S3 API :9000, консоль :9001"]
        INIT["minio-init (one-shot)<br/>бакет + публичное чтение"]
        PG["videorender-postgres<br/>профиль postgres (опция)"]
    end
    VOL1[("templates-data")] --- API
    VOL2[("render-tmp")] --- API
    VOL3[("minio-data")] --- MINIO
    VOL4[("postgres-data")] --- PG
    INIT --> MINIO
    API --> MINIO
    API -.->|Templates__Provider=Postgres| PG
```

Образ API — multi-stage: SDK собирает и публикует приложение, runtime-образ несёт
ASP.NET, ffmpeg, шрифты и Chromium. Аудиодорожки генерируются ffmpeg при сборке образа.
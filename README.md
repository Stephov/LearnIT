# LearnIT

Локальный учебный сайт: ниша → вопрос → ответ → оценка. Интерфейс на русском.

Путь проекта: `D:\Step\Programs\_WEB\LearnIT`

Рядом в `D:\Step\Programs\_WEB` проекта **ReactAnton не оказалось**, поэтому стек такой:

- React (Vite) — фронтенд
- ASP.NET Core Web API (.NET 10) — бэкенд
- SQLite — история вопросов, ответов и вердиктов

MAUI не используется.

## Как открыть в Visual Studio

File → Open → Project/Solution (или двойной щелчок):

`D:\Step\Programs\_WEB\LearnIT\LearnIT.slnx`

Нужна Visual Studio 2022 17.13+ / VS 2026 с поддержкой XML-solution (`.slnx`). В Solution Explorer: **backend** (`LearnIT.Api`), **frontend** (`LearnIT.Web`), README. После `npm run build` F5 открывает весь сайт на `http://localhost:5088`. Для правки UI без сборки — `npm run dev`.

## Как запустить

Обычный режим — **один процесс**, один URL. Сборка фронтенда копируется в `backend\wwwroot`, Kestrel отдаёт и API, и сайт.

```powershell
cd D:\Step\Programs\_WEB\LearnIT\frontend
npm install
npm run build

cd D:\Step\Programs\_WEB\LearnIT\backend
dotnet restore
dotnet run
```

Сайт и API: **http://localhost:5088**  
Проверка: `http://localhost:5088/api/health`  
База: `backend\App_Data\learnit.db` (создаётся сама).

`dotnet build` копирует `frontend\dist` → `backend\wwwroot`, если `dist` уже собран.

### Разработка (Vite + два процесса)

CORS и прокси на `5173` остаются. API на `5088`, Vite проксирует `/api`.

```powershell
cd D:\Step\Programs\_WEB\LearnIT\backend
dotnet run
```

```powershell
cd D:\Step\Programs\_WEB\LearnIT\frontend
npm run dev
```

Сайт: `http://localhost:5173`

## Локальный CI/CD (publish)

Сборка фронтенда + `dotnet publish -c Release` в папку `publish\` (рядом с решением). **App_Data\learnit.db не затирается.** Windows Service не ставится.

```powershell
cd D:\Step\Programs\_WEB\LearnIT
.\publish-local.ps1
.\publish-local.ps1 -Restart
```

Каталог: `D:\Step\Programs\_WEB\LearnIT\publish`  
Сайт: **http://localhost:5088**  
Другой каталог: `.\publish-local.ps1 -Output D:\Step\Programs\_WEB\LearnIT-run`

`-Restart` останавливает `LearnIT.Api.exe`, публикует и запускает опубликованный exe.

### Production: ключи и URL

`dotnet user-secrets` действует только при `ASPNETCORE_ENVIRONMENT=Development`. У опубликованного exe скрипт ставит **Production** — задайте переменные окружения **до** запуска (или в той же сессии, что `-Restart`):

```powershell
$env:XAI_API_KEY = "ваш-xai-ключ"
$env:CURSOR_API_KEY = "ваш-cursor-ключ"
$env:ASPNETCORE_URLS = "http://localhost:5088"
$env:ASPNETCORE_ENVIRONMENT = "Production"
cd D:\Step\Programs\_WEB\LearnIT\publish
.\LearnIT.Api.exe
```

| Переменная | Зачем |
|---|---|
| `XAI_API_KEY` | xAI HTTP (первый путь) |
| `CURSOR_API_KEY` | запасной Cursor CLI |
| `XAI_MODEL` | по умолчанию `grok-4-latest` |
| `XAI_TIMEOUT_SECONDS` | лимит xAI, 60 с |
| `CURSOR_POLL_SECONDS` | лимит CLI, 180 с |
| `CURSOR_CLI_PATH` | путь к `cursor-agent.cmd`, если не в PATH |
| `ASPNETCORE_URLS` | `http://localhost:5088` |
| `ASPNETCORE_ENVIRONMENT` | `Production` для publish |

База опубликованного сайта: `publish\App_Data\learnit.db`. При первой публикации скрипт копирует существующий `backend\App_Data\learnit.db`, если в `publish` базы ещё нет.

## Как пользоваться

1. **Ниша** — по умолчанию C#. Меняется выбором в списке.
2. **Случайный вопрос** — случайный вопрос из банка этой ниши.
3. **Вопрос из банка** — выпадающий список коротких названий; выбор подставляет полный текст в «Вопрос». Список обновляется после добавления, правки и удаления.
4. **Сгенерировать новый вопрос** — сразу вызывает LLM (или запасной senior-шаблон) и **сохраняет вопрос и эталон в банк**. Глубина эталона зависит от вопроса: простой «что вернёт код» — результат и почему (1–2 раздела, без обязательной таблицы); концепция/сравнение — до глубины 3 (Что/Где/Когда, до трёх разделов, таблица/код по необходимости). **Прервать** отменяет HTTP-запрос.
5. **Добавить вопрос** — режим добавления: поля «Вопрос» и «Эталон» становятся редактируемыми, «Ответить» отключена. **Сохранить вопрос** — оба поля обязательны. **Отменить** выходит из режима.
6. **Ответить** активна только при непустом ответе вне режимов добавления и правки. Вставка из браузера/Word в «Ответ» и эталон переводит HTML (таблица, заголовки, списки, код) в Markdown; предпросмотр показывает таблицу GFM.
7. **Посмотреть ответ** — эталон текущего вопроса. Вопросы и эталоны рисуются как Markdown: жирные заголовки, абзацы, таблицы, блоки `csharp`.
8. **Изменить** — правка текста и эталона текущего вопроса из банка (предпросмотр Markdown). **Сохранить изменения** пишет в SQLite. **Удалить** — с подтверждением. Отдельного экрана «все вопросы» нет; выбор — список «Вопрос из банка».

Эталоны банка — Markdown, thesis-first. **Глубина 3 не обязательна** для простых вопросов («Что вернёт код?» — результат, затем почему). Концепция/сравнение: **Что / Где / Когда**, до трёх разделов, небольшая таблица и ` ```csharp ` по необходимости. Без лозунгов. Файлы: `backend\Data\*.md`. При старте API seed-эталоны перезаписываются в SQLite; прочие эталоны нормализуются (заборы кода). LLM generate/grade подстраивают глубину под вопрос.

В нише C# сейчас 12 собеседовательных вопросов. После смены **текста** вопроса (не эталона) удалите `backend\App_Data\learnit.db` или поправьте формулировку вручную — матч идёт по точному тексту.

## LLM: xAI HTTP, затем Cursor CLI

«Сгенерировать новый вопрос», «Сгенерировать ответ» и оценка «Ответить»:

1. **xAI** — OpenAI-compatible `POST https://api.x.ai/v1/chat/completions`, ключ `XaI:ApiKey` (user-secrets). Модель по умолчанию `grok-4-latest` (алиас; задать `XaI:Model`). Таймаут **60 с** (`XaI:TimeoutSeconds`, не длиннее `Cursor:PollSeconds`).
2. **Cursor Agent CLI** — запасной путь, если xAI нет ключа, HTTP 401/429/5xx, пустой ответ или таймаут. `cursor-agent -p --mode ask`, ключ `Cursor:ApiKey` только через env процесса, не argv.

Ключи **не коммитить**.

```powershell
cd D:\Step\Programs\_WEB\LearnIT\backend
dotnet user-secrets set "XaI:ApiKey" "вставьте-xai-ключ"
dotnet user-secrets set "Cursor:ApiKey" "вставьте-cursor-ключ"
```

`UserSecretsId`: `a7f3c8e1-6b24-4d9e-9f11-2c4e6a8b0d12`.

| Переменная | user-secrets | Зачем |
|---|---|---|
| `XAI_API_KEY` | `XaI:ApiKey` | **первый** путь, chat/completions |
| `XAI_MODEL` | `XaI:Model` | по умолчанию `grok-4-latest` |
| `XAI_TIMEOUT_SECONDS` | `XaI:TimeoutSeconds` | лимит xAI, **60 с** |
| `CURSOR_API_KEY` | `Cursor:ApiKey` | запасной CLI |
| `CURSOR_CLI_PATH` | `Cursor:CliPath` | путь к `cursor-agent.cmd` |
| `CURSOR_POLL_SECONDS` | `Cursor:PollSeconds` | лимит CLI, **180 с** (45–86400) |

Код: `CompositeLlmClient.cs`, `OpenAiCompatibleLlmClient.cs`, `CursorCliAgentClient.cs`. В логах: какой путь сработал и почему fallback.

**Сгенерировать ответ** — только в режиме «Добавить вопрос», рядом с «Посмотреть ответ».

Третий путь OpenAI (`OPENAI_API_KEY`) остаётся после xAI и Cursor. Без ключей — запасные вопросы и эвристика.

## Логи

Консоль:

- входящие API: `HTTP api METHOD /path -> status`;
- xAI: `LLM route: xAI HTTP first. model=…`; fallback: `LLM fallback: xAI HTTP failed (HTTP 401|timeout|…). Trying Cursor Agent CLI.`;
- Cursor CLI: `Cursor CLI start path=… mode=ask` (ключ не логируется); `Cursor CLI finished … durationMs=… elapsed=Ns`.

Отдельно логируется, почему «Сгенерировать новый вопрос» пошёл в LLM или в запасной путь.

Где смотреть: консоль `dotnet run` или окно Output в Visual Studio (ASP.NET Core / Debug). Файловых логов нет.

`GET http://localhost:5088/api/health` — `llmRoute` (`xai-http -> cursor-cli`), `xaiApiKeyPresent`, `llmKeySource`, `cursorCliPath` (без значений ключей).

Значения ключей в логи не пишутся — только `present`/`absent` и имя переменной.

## API

- `GET /api/niches`
- `GET /api/questions?nicheId=csharp` — банк вопросов и эталонов
- `POST /api/questions` — добавить вопрос в банк
- `PUT /api/questions/{id}` — править вопрос и эталон
- `DELETE /api/questions/{id}` — удалить из банка
- `POST /api/questions/select` — тело: `nicheId`, `generateNew`, `contextQuestion`, `questionId` (выбор из банка по id)
- `POST /api/questions/generate-expected` — тело: `nicheId`, `text`; LLM пишет эталон и сохраняет в банк
- `GET /api/llm/progress` — фаза CLI, `runStatus`, `elapsedSeconds`, `remainingSeconds`
- `POST /api/llm/abort` — отмена текущего `cursor-agent` (плюс AbortController на клиенте)
- `POST /api/attempts/{id}/answer`
- `GET /api/attempts/{id}/expected` — эталон текущего вопроса
- `GET /api/health` — `llmConfigured`, `llmProvider`, `cursorApiKeyPresent`

## Что ещё не сделано

- Нет входа пользователя: история общая на эту установку.
- Нет стриминга LLM и оценки по рубрикам сложнее JSON `correct|partial|incorrect`.
- Репозиторий GitHub/Origin не создавался — локальная папка и есть результат.

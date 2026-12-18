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

Нужна Visual Studio 2022 17.13+ / VS 2026 с поддержкой XML-solution (`.slnx`). В Solution Explorer: **backend** (`LearnIT.Api`), **frontend** (`LearnIT.Web`), README. F5 — API; сайт — `npm run dev` у `LearnIT.Web`.

## Как запустить

Нужны **два терминала**. Сначала бэкенд, затем фронтенд. Можно открыть `LearnIT.slnx` и запускать API из Visual Studio.

### 1. Бэкенд

```powershell
cd D:\Step\Programs\_WEB\LearnIT\backend
dotnet restore
dotnet run
```

API: `http://localhost:5088`  
Проверка: `http://localhost:5088/api/health`

База создаётся автоматически: `backend\App_Data\learnit.db`.

### 2. Фронтенд

```powershell
cd D:\Step\Programs\_WEB\LearnIT\frontend
npm install
npm run dev
```

Сайт: `http://localhost:5173`  
Vite проксирует `/api` на бэкенд `5088`.

## Как пользоваться

1. **Ниша** — по умолчанию C#. Меняется выбором в списке.
2. **Случайный вопрос** — случайный вопрос из банка этой ниши.
3. **Вопрос из банка** — выпадающий список коротких названий; выбор подставляет полный текст в «Вопрос». Список обновляется после добавления, правки и удаления.
4. **Сгенерировать новый вопрос** — сразу вызывает LLM (или запасной senior-шаблон) и **сохраняет вопрос и развёрнутый эталон в банк**. Эталон обязан совпадать по глубине с `Data/*.md` (Что/Где/Когда, шесть разделов, таблица, `csharp`); короткий ответ LLM отбрасывается. Генерация — Senior, не junior-определения.
5. **Добавить вопрос** — режим добавления: поля «Вопрос» и «Ответ» (эталон) становятся редактируемыми, «Ответить» отключена. **Сохранить вопрос** — оба поля обязательны. **Отменить** выходит из режима.
6. **Ответить** активна только при непустом ответе вне режима добавления.
7. **Посмотреть ответ** — эталон текущего вопроса. Вопросы и эталоны рисуются как Markdown: жирные заголовки, абзацы, таблицы, блоки `csharp`.
8. **Показать все вопросы** — банк: править текст и эталон, предпросмотр Markdown, удалить. Изменения пишутся в SQLite.

Эталоны банка — Markdown, каждый файл начинается с **Что / Где / Когда** (механизм, место, момент исполнения), затем разделы 1–6, таблицы, `csharp`. Без лозунгов. Файлы: `backend\Data\*.md`. При старте API seed-эталоны перезаписываются в SQLite. LLM generate/grade требуют тот же thesis-first формат.

В нише C# сейчас 12 собеседовательных вопросов. После смены **текста** вопроса (не эталона) удалите `backend\App_Data\learnit.db` или поправьте формулировку вручную — матч идёт по точному тексту.

## Cursor Agent CLI (`CURSOR_API_KEY`)

«Сгенерировать новый вопрос», «Сгенерировать ответ» и оценка «Ответить» идут в **локальный Cursor Agent CLI** (`cursor-agent -p --mode ask`), не в Cloud Agents `POST /v1/agents`. `--mode ask` — только чтение, без правок репозитория. OpenAI **не нужен**, когда есть `CURSOR_API_KEY`.

Ключ **не коммитить**. В argv CLI он **не** передаётся — только env процесса.

### Как задать ключ на Windows (рекомендуется user-secrets)

```powershell
cd D:\Step\Programs\_WEB\LearnIT\backend
dotnet user-secrets init
dotnet user-secrets set "Cursor:ApiKey" "вставьте-ключ-сюда"
```

`UserSecretsId` уже есть в `LearnIT.Api.csproj`. Секреты:

`%APPDATA%\Microsoft\UserSecrets\a7f3c8e1-6b24-4d9e-9f11-2c4e6a8b0d12\secrets.json`

CLI по умолчанию: `%LOCALAPPDATA%\cursor-agent\cursor-agent.cmd`. Workspace — корень репозитория LearnIT. Таймаут **18000 с** (`Cursor:PollSeconds`).

| Переменная | user-secrets | Зачем |
|---|---|---|
| `CURSOR_API_KEY` | `Cursor:ApiKey` | **обязателен** для CLI |
| `CURSOR_CLI_PATH` | `Cursor:CliPath` | полный путь к `cursor-agent.cmd` |
| `CURSOR_CLI_WORKSPACE` | `Cursor:CliWorkspace` | каталог `--workspace` |
| `CURSOR_MODEL` | `Cursor:Model` | `--model`, иначе дефолт аккаунта |
| `CURSOR_POLL_SECONDS` | `Cursor:PollSeconds` | лимит ожидания CLI, **18000 с** (45–86400) |

Код: `backend\Services\CursorCliAgentClient.cs`. По завершении UI «Готово за N с»; консоль: `durationMs` и `elapsed=Ns`.

**Сгенерировать ответ** — только в режиме «Добавить вопрос», рядом с «Посмотреть ответ».

Запасной путь OpenAI (`OPENAI_API_KEY` / `LEARNIT_LLM_API_KEY`) остаётся, если CLI не настроен. Без ключей — запасные вопросы и эвристика.

## Логи

Консоль:

- входящие API: `HTTP api METHOD /path -> status`;
- Cursor CLI: `Cursor CLI start path=… mode=ask` (ключ не логируется); `Cursor CLI finished … durationMs=… elapsed=Ns`;
- OpenAI-compatible, если CLI не дал текст и задан OPENAI-ключ.

Отдельно логируется, почему «Сгенерировать новый вопрос» пошёл в LLM или в запасной путь.

Где смотреть: консоль `dotnet run` или окно Output в Visual Studio (ASP.NET Core / Debug). Файловых логов нет.

`GET http://localhost:5088/api/health` — `llmRoute: cursor-cli`, `llmKeySource`, `cursorCliPath` (без значений ключей).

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
- `POST /api/attempts/{id}/answer`
- `GET /api/attempts/{id}/expected` — эталон текущего вопроса
- `GET /api/health` — `llmConfigured`, `llmProvider`, `cursorApiKeyPresent`

## Что ещё не сделано

- Нет входа пользователя: история общая на эту установку.
- Нет стриминга LLM и оценки по рубрикам сложнее JSON `correct|partial|incorrect`.
- Репозиторий GitHub/Origin не создавался — локальная папка и есть результат.

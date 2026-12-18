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

## Cursor Cloud Agents (`CURSOR_API_KEY`)

«Сгенерировать новый вопрос» и оценка «Ответить» идут в **Cursor Cloud Agents API** (`https://api.cursor.com/v1/agents`), если задан ключ сервиса. OpenAI **не нужен**, когда есть Cursor.

Ключ **не коммитить**. Вставить его только локально, не в чат.

### Как задать ключ на Windows (рекомендуется user-secrets)

В PowerShell, ключ вставляете только у себя на машине:

```powershell
cd D:\Step\Programs\_WEB\LearnIT\backend
dotnet user-secrets init
dotnet user-secrets set "Cursor:ApiKey" "вставьте-ключ-сюда"
```

`UserSecretsId` уже есть в `LearnIT.Api.csproj`. Секреты лежат вне репозитория:

`%APPDATA%\Microsoft\UserSecrets\a7f3c8e1-6b24-4d9e-9f11-2c4e6a8b0d12\secrets.json`

В Visual Studio: правый клик по проекту `LearnIT.Api` → **Manage User Secrets** → тот же `Cursor:ApiKey`.

Проверка без печати ключа: `dotnet user-secrets list` (значение будет видно у вас локально) или после запуска `GET http://localhost:5088/api/health` — поле `cursorApiKeyPresent: true`, `llmKeySource: CURSOR_API_KEY`.

Не кладите настоящий ключ в `launchSettings.json` (файл в git). Пустой `CURSOR_API_KEY` в launch profile **затирает** user-secrets с тем же именем, поэтому в репозитории его нет. Если очень нужно через профиль VS, добавьте переменную только в локальном профиле и не коммитьте:

```json
"CURSOR_API_KEY": "вставьте-ключ-сюда"
```

Либо разово в текущей сессии PowerShell: `$env:CURSOR_API_KEY = "вставьте-ключ-сюда"` (перед `dotnet run` / F5).

### Необязательные переменные (сборка без них проходит)

Cloud Agents API умеет стартовать **без репозитория**. Если ваш аккаунт требует репозиторий или вы хотите гонять один и тот же агент:

| Переменная | user-secrets ключ | Зачем |
|---|---|---|
| `CURSOR_API_KEY` | `Cursor:ApiKey` | **обязателен** для вызова Cursor |
| `CURSOR_AGENT_ID` | `Cursor:AgentId` | уже существующий агент `bc-...`; иначе API создаст no-repo агента |
| `CURSOR_REPO_URL` | `Cursor:RepoUrl` | GitHub/GitLab URL, только если create без repo отклоняют |
| `CURSOR_REPO_REF` | `Cursor:StartingRef` | ветка, по умолчанию `master` |
| `CURSOR_MODEL` | `Cursor:Model` | id из `GET /v1/models`, иначе дефолт аккаунта |
| `CURSOR_API_BASE_URL` | `Cursor:BaseUrl` | по умолчанию `https://api.cursor.com` |
| `CURSOR_POLL_SECONDS` | `Cursor:PollSeconds` | лимит ожидания Cloud Agent, сейчас **18000 с** (45–86400) |

Пример:

```powershell
dotnet user-secrets set "Cursor:AgentId" "bc-........"
dotnet user-secrets set "Cursor:RepoUrl" "https://github.com/org/repo"
```

Код: `backend\Services\CursorCloudAgentClient.cs` (HTTP `POST /v1/agents`, `POST /v1/agents/{id}/runs`, опрос `GET .../runs/{runId}`). RUNNING leftover не отменяется.

Бюджет ожидания Cloud Agent: **18000 с** (`Cursor:PollSeconds` / `CURSOR_POLL_SECONDS`, clamp 45–86400). UI показывает фазу creating/running/polling, прошедшее время и остаток бюджета. По завершении generate/grade/эталона — «Готово за N с» (то же в консоли: `Cursor CompleteAsync ended in Ns`). Если бюджет кончился, а run ещё `RUNNING`/`CREATING` — leftover **не** отменяется; повтор продолжает опрос.

**Сгенерировать ответ** — только в режиме «Добавить вопрос», рядом с «Посмотреть ответ»: LLM пишет банк-глубинный Markdown (Что/Где/Когда, шесть разделов) и сохраняет в SQLite.

Запасной путь OpenAI (`OPENAI_API_KEY` / `LEARNIT_LLM_API_KEY`) остаётся, но **не требуется**, если задан Cursor. Без ключей UI работает на запасных вопросах и эвристике.

## Логи

Консоль:

- входящие API: `HTTP api METHOD /path -> status` (время, есть ли ключ LLM — имя переменной, не значение);
- исходящие к Cursor/OpenAI: `HTTP out METHOD url body=…` и ответ `HTTP in METHOD url -> status body=…` (тело обрезано, Bearer/ключи вырезаны);
- опрос агента: `Cursor poll status=RUNNING|FINISHED|… elapsed=…`; по завершении `Cursor run finished … elapsed=Ns` и `Cursor CompleteAsync ended in Ns`.

Отдельно логируется, почему «Сгенерировать новый вопрос» пошёл в LLM или в запасной путь.

Где смотреть: консоль `dotnet run` или окно Output в Visual Studio (ASP.NET Core / Debug). Файловых логов нет.

`GET http://localhost:5088/api/health` — `llmKeyPresent`, `llmKeySource`, `cursorApiKeyPresent` (без значений ключей).

Значения ключей в логи не пишутся — только `present`/`absent` и имя переменной.

## API

- `GET /api/niches`
- `GET /api/questions?nicheId=csharp` — банк вопросов и эталонов
- `POST /api/questions` — добавить вопрос в банк
- `PUT /api/questions/{id}` — править вопрос и эталон
- `DELETE /api/questions/{id}` — удалить из банка
- `POST /api/questions/select` — тело: `nicheId`, `generateNew`, `contextQuestion`, `questionId` (выбор из банка по id)
- `POST /api/questions/generate-expected` — тело: `nicheId`, `text`; LLM пишет эталон и сохраняет в банк
- `GET /api/llm/progress` — фаза Cloud Agent, `runStatus`, `remainingSeconds`
- `POST /api/attempts/{id}/answer`
- `GET /api/attempts/{id}/expected` — эталон текущего вопроса
- `GET /api/health` — `llmConfigured`, `llmProvider`, `cursorApiKeyPresent`

## Что ещё не сделано

- Нет входа пользователя: история общая на эту установку.
- Нет стриминга LLM и оценки по рубрикам сложнее JSON `correct|partial|incorrect`.
- Репозиторий GitHub/Origin не создавался — локальная папка и есть результат.

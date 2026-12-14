# Capri — статус, запуск и задачи

Цель: написать в чат «открой ютуб» / «нажми 7», и ассистент сам это сделает на Windows.

## 1. Что уже работает (проверено вживую)
- Клиент (Avalonia) -> `Capri.Server :5000` -> Groq -> ответ в чате.
- Роутер `AiRouter`: классификатор CHAT / PC_ACTION.
- PC_ACTION: сервер Димы `UiTreeApi :5001` отдаёт дерево окна, Groq возвращает `{"action":"click","x":..,"y":..}`, сервер кликает.
- Тест: «Нажми 7» при открытом Калькуляторе -> на экране 7 (~1 сек).
- Окна самого Capri игнорируются при выборе целевого окна.

Не работает пока: открыть сайт / программу, ввести текст, горячие клавиши, несколько шагов подряд, путь через скриншот (Ollama слишком медленная на CPU).

## 2. Как запустить всё (каждый шаг в отдельном окне)
1. Главный сервер: Rider -> `Capri2/Capri2.sln` -> Shift+F10. Нужен `Capri2/Capri.Server/appsettings.Development.json` с ключом Groq (шаблон `appsettings.Development.example.json`, КОПИЯ без `.example`, в git не попадает).
2. Сервер Димы: `dotnet run --project backend-dima\UiTreeApi` (порт 5001).
3. Клиент: открыть `frontend-bohdan/AICompanion.slnx`, запустить.
4. Проверка: `http://localhost:5000/api/v1/health` -> `{"status":"ok","port":5000}`; в чате «Нажми 7» при открытом Калькуляторе.
Остановка: `Stop-Process -Name Capri.Server,UiTreeApi`.

## 3. Структура репо
- `Capri2/Capri.Server/` — главный сервер, `Routing/AiRouter.cs` (логика), `Routing/Clients.cs` (Groq/Ollama/Dima), `Prompts/*.txt` (промпты), `appsettings.json` (адреса и модели).
- `backend-dima/UiTreeApi/` — дерево окна, скриншот, клик (Windows UI Automation).
- `frontend-bohdan/` — клиент Avalonia.

Контракты:
- `POST :5000/api/v1/chat/messages` `{"message","conversationId"}` -> `{"messageId","content","status":"Completed|Failed"}`
- `GET :5001/api/v1/ui-tree` -> `{"window","elements":[{"name","type","x","y"}]}` (x,y = центр, физические пиксели)
- `GET :5001/api/v1/screenshot` -> PNG
- `POST :5001/api/v1/click` `{"x","y"}`

## 4. Задачи по людям

### Группа A — «Открой ютуб» (главная цель, делать первой)
Добавить действия, которые не требуют клика:
- `{"action":"open_url","url":"https://youtube.com"}`
- `{"action":"launch_app","name":"notepad"}`

| Кто | Задача | Готово, когда |
|---|---|---|
| Эрик (+ ИИ) | В `AiRouter.cs` разбирать поле `action`: `click` / `open_url` / `launch_app` и вызывать нужный эндпоинт Димы. Для `open_url` и `launch_app` дерево не запрашивать. | «Открой ютуб» открывает youtube.com |
| Дима | Эндпоинты в `UiTreeApi`: `POST /api/v1/open` `{"url"}` (только http/https, `Process.Start` с UseShellExecute) и `POST /api/v1/launch` `{"name"}` (белый список: notepad, calc, chrome, explorer и т.п.). Ошибка 400 на остальное. | `curl` на `/open` открывает сайт, неизвестное приложение даёт 400 |
| Илья | Обновить `Prompts/classifier.txt` и `Prompts/pc_action.txt`: «открой ютуб» -> `open_url`, «открой блокнот» -> `launch_app`, «нажми 7» -> `click`. Только чистый JSON, без markdown. Минимум 8 примеров (рус/укр/англ). | 20 тестовых фраз дают валидный JSON и верное действие |
| Богдан | В клиенте поднять таймаут `HttpClient` до 120 с; кнопка «Тест Автопилота» отправляет «Нажми 7». | кнопка работает, длинные запросы не обрываются |

### Группа B — ввод текста и клавиши
- `{"action":"type_text","text":"привет"}` и `{"action":"hotkey","keys":"ctrl+c"}`.
- Дима: `POST /api/v1/type`, `POST /api/v1/hotkey`. Эрик: роутер. Илья: промпты.

### Группа C — несколько шагов
- Формат ответа модели `{"steps":[{...},{...}]}`, роутер выполняет по порядку с паузой между шагами.
- Пример: «открой ютуб и найди котиков» = `open_url` на `youtube.com/results?search_query=котики`.
- Эрик: цикл по шагам. Илья: промпт с массивом шагов.

### Группа D — безопасность
- `open_url` только http/https; `launch_app` только из белого списка.
- Подтверждение в чате для опасных действий («удали», «закрой без сохранения»): Богдан (кнопка), Эрик (ответ «нужно подтверждение»).

### Группа E — путь через скриншот (игры, окна без дерева)
- Подобрать лёгкую vision-модель для Ollama (4–8B) или запускать на GPU. Сейчас `qwen3.8:27b` на CPU не успевает за 120 с.
- Прописать модель в `appsettings.json` -> `Ollama:Model`. Проверить, что координаты в пикселях экрана.

## 5. Как продолжить с любым ИИ (вставить в начало чата)
> Проект Capri: репозиторий https://github.com/AIkyberna/MainRepository. Прочитай `docs/ROADMAP.md`, `Capri2/Capri.Server/Routing/AiRouter.cs`, `Capri2/Capri.Server/Routing/Clients.cs` и `Capri2/Capri.Server/Prompts/*.txt`. Мы делаем группу <A/B/C/D/E> из раздела «Задачи по людям». Мой участок: <Эрик/Дима/Илья/Богдан>. Сделай только его, проверь сборкой (`dotnet build`) и коротко скажи, как проверить руками.

## 6. Известные грабли
- Ключ Groq лежит только в `appsettings.Development.json` (в `.gitignore`). Если сервер пишет «Groq:ApiKey не задан», проверь, что файл не называется `.example.json`.
- Порт 5000 — главный сервер, 5001 — сервер Димы.
- Окно цели должно быть видно и не перекрыто клиентом, иначе клик попадёт не туда.
- Модель `llama-3.1-8b-instant` у Groq удалена. Сейчас `openai/gpt-oss-20b`.
- Консоль PowerShell 5.1 ломает кириллицу и кавычки в JSON; для тестов пиши JSON в файл и отправляй `curl.exe --data-binary "@file"`.

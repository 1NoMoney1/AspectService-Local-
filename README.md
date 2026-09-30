# AspectService - цифровой двойник насосного агрегата

Учебный проект по дисциплине «Интеллектуальные технологии в CALS» (СПбГУТ).

**Тема:** «Цифровой двойник девайса на базе системы комплексного моделирования».

**Теоретическая основа:** Верхова Г. В., Акимов С. В. «Параметрические геоинформационные
модели» // XXVII Международная конференция по мягким вычислениям и измерениям (SCM'2024).

Исходный каркас решения взят из репозитория преподавателя
[sergeiakimov/AspectService](https://github.com/sergeiakimov/AspectService).

## Идея

Цифровой двойник - это параметрическая модель устройства: объект описывается
объединением параметров по аспектам, `P = ⋃ P_A(i)`. Каждый параметр состоит из трёх частей:

```
P = ⟨ P_Core, P_C, P_t ⟩
```

- `P_Core` - ядро: имя, тип, значение, min, max, значение по умолчанию, размерность;
- `P_C` - сопряжение: экспертное значение `ve`, измеренное или вычисленное `vm`,
  невязка `Δ = f_M(ve, vm)`, мера `M`, оператор сопряжения `C`;
- `P_t` - темпоральная часть: текущее значение и история, которая фиксируется по таймеру
  или при изменении больше чем на `Δ_min`.

Вторичные параметры вычисляет оператор `Eval` из первичных параметров и параметров
дочерних подсистем. Над параметрической моделью стоит квалиметрическая: она оценивает
каждый параметр по невязке как *норма*, *предупреждение* или *критично*.

В качестве объекта взята насосная станция из двух двигателей насосов. Первый насос передаёт
данные по MQTT, второй опрашивается по Modbus TCP; параметры станции вычисляются по насосам. Подробное соответствие формул статьи классам и
параметры двигателя описаны в [docs/model.md](docs/model.md).

## Архитектура

```
AspectService.API             ASP.NET Core Web API: контроллеры, прикладные сервисы (Services/)
 ├── AspectService.Domain          модель двойника, невязка, квалиметрия, интерфейсы-«порты»
 └── AspectService.Infrastructure  хранение в JSON, симуляторы, адаптеры MQTT и Modbus TCP
      └── AspectService.Domain

AspectService.Domain.Tests          тесты доменной модели (папка решения Tests/Domain)
AspectService.Infrastructure.Tests  тесты инфраструктуры, в том числе сквозные через MQTT (Tests/Infrastructure)
AspectService.API.Tests             тесты REST API на запущенном сервисе (Tests/API)
```

Что где лежит:

| Каталог | Содержимое |
|---|---|
| `AspectService.Domain/Model` | параметрическая и квалиметрическая модели (`ComplexModel`, `TwinObject`, `Parameter`, …) |
| `AspectService.Domain/Abstractions` | интерфейсы `ITwinRepository`, `IDeviceAdapter`, `IHistoryStore`, `ITwinSettingsStore` |
| `AspectService.Infrastructure/Configuration` | загрузка двойника из JSON, разбор формул Eval |
| `AspectService.Infrastructure/Mqtt` | адаптер MQTT, схема топиков, встроенный брокер |
| `AspectService.Infrastructure/Modbus` | протокол Modbus TCP: сервер, клиент, адаптер |
| `AspectService.Infrastructure/Simulation` | модель двигателя и симуляторы: MQTT (`pump-01`) и Modbus TCP (`pump-02`) |
| `AspectService.Infrastructure/Persistence` | хранилище двойников в памяти, история параметров и изменённые настройки в JSON |
| `AspectService.API/Controllers` | REST-эндпоинты: двойники, параметры, симулятор |
| `AspectService.API/Services` | `TwinService` (доступ к двойникам под блокировкой), `TwinIngestionService` (приём измерений), `TwinHistoryService` (сохранение и восстановление истории) |
| `AspectService.API/Contracts` | запросы и ответы API |
| `AspectService.API/Twins` | описания двойников: `pump-01.json`, `pump-02.json`, `station-01.json` |

`Domain` ни от чего не зависит. `Infrastructure` реализует интерфейсы домена.
`API` связывает всё вместе и публикует REST-эндпоинты.

Поток данных:

```
PumpMotorSimulator (pump-01) ──MQTT──▶ брокер ──▶ MqttDeviceAdapter ───┐
ModbusPumpSimulator (pump-02) ◀──Modbus TCP── ModbusDeviceAdapter ───────┴─▶ TwinIngestionService
                                                                          │
                                                                     TwinService
                                                                          │
          vm → фиксация в историю (P_t) → Δ → Eval → Eval станции по P_sub → квалиметрия
                                                                          │
                                                               REST API / Swagger
```

## План работ

- [x] **Шаг 1.** Базовая версия: каркас преподавателя, README, описание модели, CI.
- [x] **Шаг 2.** Доменная модель (`Domain/Model`) и unit-тесты, включая восстановление значения параметра на заданный момент времени.
- [x] **Шаг 3.** Infrastructure: интерфейсы-«порты» в Domain, хранилище в памяти, симулятор двигателя с внедрением неисправностей, MQTT-адаптер, встроенный брокер, описание двойника в `Twins/pump-01.json`, `docker-compose.yml` с Mosquitto.
- [x] **Шаг 4.** API: сервис приёма измерений, контроллеры (в том числе значение параметра на заданный момент), подключение инфраструктуры в `Program.cs`, удаление шаблонного `WeatherForecast`.
- [x] **Шаг 5.** Хранение истории (сначала в SQLite, на шаге 7 заменено на JSON): история и состояние двойника восстанавливаются после перезапуска, в памяти держится только недавнее окно.
- [x] **Шаг 6.** Второй протокол (Modbus TCP), насосная станция с подсистемами `pump-01` и `pump-02`, `Eval` по `P_sub` (`sum`, `avg`, `min`, `max`, `count`), оценка станции с учётом подсистем.
- [x] **Шаг 7.** Всё хранится в JSON: история вместо SQLite пишется в файлы JSON Lines, экспертные значения и критерии, изменённые через API, сохраняются в JSON и переживают перезапуск.

## Запуск

Нужен [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet build AspectService.sln
dotnet test AspectService.sln
dotnet run --project AspectService.API --launch-profile http
```

Swagger UI откроется по адресу <http://localhost:5266/swagger>. В режиме Development
сервис сам запускает встроенный брокер MQTT и оба симулятора, так что через секунду
после старта у `pump-01`, `pump-02` и станции `station-01` появляются данные. Примеры запросов есть
в `AspectService.API/AspectService.API.http`.

### Эндпоинты

| Метод и путь | Назначение |
|---|---|
| `GET /api/twins` | список двойников с общей оценкой |
| `GET /api/twins/{twinId}` | аспекты и параметры: ve, vm, Δ, текущее значение, оценка |
| `GET /api/twins/{twinId}/quality` | квалиметрическая оценка по всем параметрам |
| `GET /api/twins/{twinId}/parameters/{parameterId}` | один параметр: P_Core, P_C, P_t и оценка |
| `GET .../parameters/{parameterId}/history?from=&to=` | история значений |
| `GET .../parameters/{parameterId}/value?at=` | значение на заданный момент (интерполяция истории) |
| `PUT .../parameters/{parameterId}/expert` | задать экспертное значение ve |
| `PUT .../parameters/{parameterId}/criterion` | задать пороги оценки |
| `DELETE .../parameters/{parameterId}/criterion` | удалить критерий |
| `GET /api/simulators` | симуляторы и их протоколы |
| `PUT /api/simulators/{deviceId}/fault` | внедрить неисправность в устройство |

Ошибки возвращаются в формате ProblemDetails: 404, если двойник или параметр не найден,
400, если запрос нарушает ограничения модели (например, ve вне `[vmin; vmax]`).

### Демонстрация

1. Запустить сервис и открыть Swagger.
2. `GET /api/twins/station-01/quality` - станция и оба насоса в норме.
3. `PUT /api/simulators/pump-02/fault` с телом `{ "fault": "Overload" }` - через секунду ток
   и мощность второго насоса становятся Critical, суммарная мощность станции - Warning,
   станция в целом - Critical; за несколько минут обмотка нагревается до Warning.
4. `PUT /api/simulators/pump-02/fault` с телом `{ "fault": "None" }` - ток возвращается в норму,
   температура снижается постепенно.
5. `GET /api/twins/pump-02/parameters/winding_temperature/history` - история нагрева.

### Брокер MQTT

Есть два варианта:

- **Встроенный брокер** (MQTTnet) запускается внутри сервиса при `Mqtt:EmbeddedBroker=true`.
  Docker не нужен; брокер принимает подключения только с локального компьютера.
- **Mosquitto** из `docker-compose.yml`:

  ```bash
  docker compose up -d
  ```

  Сервису при этом нужен `Mqtt:EmbeddedBroker=false`, например:

  ```bash
  Mqtt__EmbeddedBroker=false dotnet run --project AspectService.API --launch-profile http
  ```

Настройки (секции `appsettings.json`):

| Параметр | По умолчанию | Назначение |
|---|---|---|
| `Mqtt:Host`, `Mqtt:Port` | `localhost`, `1883` | адрес брокера |
| `Mqtt:TopicPrefix` | `aspect/devices` | начало топиков |
| `Mqtt:EmbeddedBroker` | `false` (в Development - `true`) | запускать встроенный брокер |
| `Simulator:Enabled` | `true` | выключается, если данные публикует реальное устройство |
| `Simulator:Interval` | `00:00:01` | период опроса датчиков |
| `Simulator:Seed` | - | начальное значение генератора шума для воспроизводимых запусков |
| `ModbusSimulator:Enabled`, `ModbusSimulator:Port` | `true`, `5020` | симулятор `pump-02` с сервером Modbus TCP |
| `Modbus:Devices` | `pump-02` на `127.0.0.1:5020` | опрашиваемые устройства и карты их регистров |
| `Twins:Directory` | `Twins` | каталог с описаниями двойников |
| `Twins:SettingsDirectory` | `data/settings` | ve и критерии, изменённые через API (относительно каталога проекта API) |
| `History:Enabled` | `true` | сохранять историю в файлы |
| `History:Directory` | `data/history` | каталог истории (относительно каталога проекта API) |
| `History:MemoryRetention` | `1.00:00:00` | сколько истории держать в памяти; более старая читается из файлов |
| `History:FlushInterval` | `00:00:01` | как часто новые значения записываются в файлы |

### Хранение данных в JSON

Реляционная база не используется: всё, что сервис хранит между запусками, лежит в JSON-файлах
в каталоге `AspectService.API/data` (он в `.gitignore`).

**История параметров** - файлы [JSON Lines](https://jsonlines.org/), по файлу на параметр и сутки (UTC).
Каждая строка - одно зафиксированное значение в том же формате, что и сообщение MQTT:

```
data/history/pump-01/winding_temperature/2026-09-30.jsonl
{"timestamp":"2026-09-30T12:00:00.1234567Z","value":80.4}
{"timestamp":"2026-09-30T12:00:10.1181044Z","value":80.9}
```

Новые значения дописываются в конец файла, поэтому запись не зависит от объёма истории. При запуске
сервис загружает историю за последние сутки и восстанавливает текущее состояние двойника, поэтому
после перезапуска `GET /api/twins/pump-01` сразу показывает последние известные значения. Старую
историю можно удалять целыми файлами за ненужные сутки.

**Изменённые настройки** - экспертные значения и критерии, заданные через `PUT .../expert`,
`PUT .../criterion` и `DELETE .../criterion`, сохраняются в `data/settings/{twinId}.json` с теми же
полями, что в описании двойника, и применяются поверх описания при запуске:

```json
{
  "twinId": "pump-01",
  "parameters": {
    "voltage": { "expert": 390, "quality": { "warning": 5, "critical": 10, "direction": "both" } }
  }
}
```

Чтобы вернуться к значениям из `Twins/pump-01.json`, достаточно удалить этот файл. Подробнее -
в [docs/model.md](docs/model.md#7-хранение-данных-в-json).

Симуляторы умеют внедрять неисправности: перегрузка, отказ охлаждения, износ подшипника,
отказ датчика напряжения. Их влияние на оценку описано в [docs/model.md](docs/model.md#6-симулятор-двигателя).

## Работа с репозиторием

- `main` - стабильная ветка, в неё попадают изменения только через pull request.
- Каждый шаг плана делается в отдельной ветке: `feature/domain-model`, `feature/mqtt-simulator` и т. д.
- На каждый push GitHub Actions собирает решение и запускает тесты (`.github/workflows/build.yml`).

Каркас импортирован из архива, поэтому у этого репозитория и репозитория преподавателя
разная история коммитов, хотя исходные файлы совпадают. Новые коммиты преподавателя
удобнее переносить по одному через `cherry-pick`:

```bash
git remote add upstream https://github.com/sergeiakimov/AspectService.git
git fetch upstream
git log --oneline upstream/master          # найти новые коммиты
git cherry-pick <хеш-коммита>
```

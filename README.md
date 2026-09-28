# AspectService — цифровой двойник насосного агрегата

Учебный проект по дисциплине «Интеллектуальные технологии в CALS» (СПбГУТ).

**Тема:** «Цифровой двойник девайса на базе системы комплексного моделирования».

**Теоретическая основа:** Верхова Г. В., Акимов С. В. «Параметрические геоинформационные
модели» // XXVII Международная конференция по мягким вычислениям и измерениям (SCM'2024).

Исходный каркас решения взят из репозитория преподавателя
[sergeiakimov/AspectService](https://github.com/sergeiakimov/AspectService).

## Идея

Цифровой двойник — это параметрическая модель устройства: объект описывается
объединением параметров по аспектам, `P = ⋃ P_A(i)`. Каждый параметр состоит из трёх частей:

```
P = ⟨ P_Core, P_C, P_t ⟩
```

- `P_Core` — ядро: имя, тип, значение, min, max, значение по умолчанию, размерность;
- `P_C` — сопряжение: экспертное значение `ve`, измеренное или вычисленное `vm`,
  невязка `Δ = f_M(ve, vm)`, мера `M`, оператор сопряжения `C`;
- `P_t` — темпоральная часть: текущее значение и история, которая фиксируется по таймеру
  или при изменении больше чем на `Δ_min`.

Вторичные параметры вычисляет оператор `Eval` из первичных параметров и параметров
дочерних подсистем. Над параметрической моделью стоит квалиметрическая: она оценивает
каждый параметр по невязке как *норма*, *предупреждение* или *критично*.

В качестве устройства взят двигатель насосного агрегата. Данные поступают от
симулятора по протоколу MQTT. Подробное соответствие формул статьи классам и
параметры двигателя описаны в [docs/model.md](docs/model.md).

## Архитектура

```
AspectService.API             ASP.NET Core Web API: контроллеры, прикладные сервисы (Services/)
 ├── AspectService.Domain          модель двойника, невязка, квалиметрия, интерфейсы-«порты»
 └── AspectService.Infrastructure  хранение, симулятор устройства, адаптер MQTT
      └── AspectService.Domain

AspectService.Domain.Tests          тесты доменной модели (папка решения Tests/Domain)
AspectService.Infrastructure.Tests  тесты инфраструктуры, в том числе сквозные через MQTT (Tests/Infrastructure)
```

Что где лежит:

| Каталог | Содержимое |
|---|---|
| `AspectService.Domain/Model` | параметрическая и квалиметрическая модели (`ComplexModel`, `TwinObject`, `Parameter`, …) |
| `AspectService.Domain/Abstractions` | интерфейсы `ITwinRepository`, `IDeviceAdapter` |
| `AspectService.Infrastructure/Configuration` | загрузка двойника из JSON, разбор формул Eval |
| `AspectService.Infrastructure/Mqtt` | адаптер MQTT, схема топиков, встроенный брокер |
| `AspectService.Infrastructure/Simulation` | модель двигателя и симулятор, публикующий показания в MQTT |
| `AspectService.Infrastructure/Persistence` | хранилище двойников в памяти |
| `AspectService.API/Twins` | описания двойников (`pump-01.json`) |

`Domain` ни от чего не зависит. `Infrastructure` реализует интерфейсы домена.
`API` связывает всё вместе и публикует REST-эндпоинты.

Поток данных (цель шагов 2–4):

```
Симулятор двигателя ──MQTT──▶ брокер ──MQTT──▶ MqttDeviceAdapter ──▶ IngestionService
                                                                          │
                     vm → фиксация в историю (P_t) → Δ → Eval → квалиметрия
                                                                          │
                                                               REST API / Swagger
```

## План работ

- [x] **Шаг 1.** Базовая версия: каркас преподавателя, README, описание модели, CI.
- [x] **Шаг 2.** Доменная модель (`Domain/Model`) и unit-тесты, включая восстановление значения параметра на заданный момент времени.
- [x] **Шаг 3.** Infrastructure: интерфейсы-«порты» в Domain, хранилище в памяти, симулятор двигателя с внедрением неисправностей, MQTT-адаптер, встроенный брокер, описание двойника в `Twins/pump-01.json`, `docker-compose.yml` с Mosquitto.
- [ ] **Шаг 4.** API: сервис приёма измерений, контроллеры, подключение инфраструктуры в `Program.cs`, удаление шаблонного `WeatherForecast`.
- [ ] **Шаг 5.** Хранение истории в SQLite, эндпоинт значения параметра на заданный момент времени.
- [ ] **Шаг 6.** Развитие: второй протокол (OPC UA или Modbus), дочерние подсистемы, `Eval` по `P_sub`.

## Запуск

Нужен [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet build AspectService.sln
dotnet test AspectService.sln
dotnet run --project AspectService.API --launch-profile http
```

Swagger UI откроется по адресу <http://localhost:5266/swagger>. Инфраструктура
(симулятор, адаптер MQTT) подключается к API на шаге 4; до этого её работу показывают
тесты `AspectService.Infrastructure.Tests`.

### Брокер MQTT

Есть два варианта:

- **Встроенный брокер** (MQTTnet) запускается внутри сервиса при `Mqtt:EmbeddedBroker=true`.
  Docker не нужен; брокер принимает подключения только с локального компьютера.
- **Mosquitto** из `docker-compose.yml`:

  ```bash
  docker compose up -d
  ```

  Сервису при этом нужен `Mqtt:EmbeddedBroker=false`.

Настройки (секции `appsettings.json`):

| Параметр | По умолчанию | Назначение |
|---|---|---|
| `Mqtt:Host`, `Mqtt:Port` | `localhost`, `1883` | адрес брокера |
| `Mqtt:TopicPrefix` | `aspect/devices` | начало топиков |
| `Mqtt:EmbeddedBroker` | `false` | запускать встроенный брокер |
| `Simulator:Enabled` | `true` | выключается, если данные публикует реальное устройство |
| `Simulator:Interval` | `00:00:01` | период опроса датчиков |
| `Simulator:Seed` | — | начальное значение генератора шума для воспроизводимых запусков |
| `Twins:Directory` | `Twins` | каталог с описаниями двойников |

Симулятор умеет внедрять неисправности: перегрузка, отказ охлаждения, износ подшипника,
отказ датчика напряжения. Их влияние на оценку описано в [docs/model.md](docs/model.md#6-симулятор-двигателя).

## Работа с репозиторием

- `main` — стабильная ветка, в неё попадают изменения только через pull request.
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

using AspectService.Infrastructure.Modbus;
using AspectService.Domain.Model;
using AspectService.Domain.Model.Coupling;

namespace AspectService.Infrastructure.Sources;

/// <summary>Привязка параметра двойника к точке данных устройства.</summary>
public sealed record SourceBinding(string TwinId, string AspectId, string ParameterId, DataSource Source)
{
    /// <summary>Подключение, через которое доступна точка: заданное в привязке или подключение с идентификатором двойника.</summary>
    public string Device => Source.Device ?? TwinId;
}

/// <summary>
/// Таблица привязок параметров к точкам данных устройств - то, что в SCADA-системах называют базой тегов.
/// Адаптеры протоколов строят по ней опрос и подписки и перестраивают их, когда привязка меняется
/// через REST API. Монолит и узел двойников заполняют таблицу по своим двойникам; шлюз сбора
/// распределённой системы получает её от узлов двойников через брокер.
/// </summary>
public sealed class SourceRegistry(ModbusDeviceDirectory? devices = null)
{
    private readonly object _gate = new();
    private Dictionary<(string TwinId, string ParameterId), SourceBinding> _bindings = new();

    /// <summary>Привязка параметра добавлена, изменена или снята: идентификаторы двойника и параметра.</summary>
    /// <remarks>Вызывается после изменения, вне блокировки таблицы.</remarks>
    public event Action<string, string>? Changed;

    /// <summary>Все привязки.</summary>
    public IReadOnlyList<SourceBinding> All
    {
        get
        {
            lock (_gate)
                return _bindings.Values.ToList();
        }
    }

    /// <summary>Привязки к точкам данных одного протокола.</summary>
    public IReadOnlyList<SourceBinding> For(string protocol) => All.Where(b => b.Source.Protocol == protocol).ToList();

    /// <summary>Другие параметры, привязанные к той же точке данных, что и <paramref name="binding"/>.</summary>
    public IReadOnlyList<SourceBinding> SharingPoint(SourceBinding binding) =>
        All.Where(other => (other.TwinId, other.ParameterId) != (binding.TwinId, binding.ParameterId) && SourceProtocols.SamePoint(binding, other, devices))
            .ToList();

    public bool TryFind(string twinId, string parameterId, out SourceBinding binding)
    {
        lock (_gate)
            return _bindings.TryGetValue((twinId, parameterId), out binding!);
    }

    /// <summary>Добавляет или заменяет привязку параметра.</summary>
    public void Set(SourceBinding binding)
    {
        lock (_gate)
        {
            var key = (binding.TwinId, binding.ParameterId);
            if (_bindings.TryGetValue(key, out var existing) && existing == binding)
                return;
            _bindings = new Dictionary<(string, string), SourceBinding>(_bindings) { [key] = binding };
        }

        Changed?.Invoke(binding.TwinId, binding.ParameterId);
    }

    /// <summary>Снимает привязку параметра.</summary>
    public void Remove(string twinId, string parameterId)
    {
        lock (_gate)
        {
            if (!_bindings.ContainsKey((twinId, parameterId)))
                return;
            var updated = new Dictionary<(string, string), SourceBinding>(_bindings);
            updated.Remove((twinId, parameterId));
            _bindings = updated;
        }

        Changed?.Invoke(twinId, parameterId);
    }

    /// <summary>Привязка параметра модели или <c>null</c>, если параметр не привязан к устройству.</summary>
    public static SourceBinding? Of(ComplexModel model, Parameter parameter) =>
        parameter.Source is { } source
            ? new SourceBinding(model.Id, model.Parametric.Aspects.First(a => a.Parameters.Contains(parameter)).Id, parameter.Id, source)
            : null;

    /// <summary>Таблица привязок первичных параметров заданных двойников.</summary>
    public static SourceRegistry FromModels(IEnumerable<ComplexModel> models, ModbusDeviceDirectory? devices = null)
    {
        var registry = new SourceRegistry(devices);
        foreach (var model in models)
        {
            foreach (var parameter in model.Parametric.Parameters)
            {
                if (Of(model, parameter) is { } binding)
                    registry._bindings[(binding.TwinId, binding.ParameterId)] = binding;
            }
        }

        return registry;
    }
}
